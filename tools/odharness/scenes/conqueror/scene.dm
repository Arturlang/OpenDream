// TGMC Conqueror (King strain) visuals, copied from the game (T78): castes/king/abilities_conqueror.dm,
// effects/particle_holder.dm, xenomorph/abilities.dm (xeno_warning). Game icons, states cut out.
// Mobs are objs with the xeno's KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE and pixel_x -16.
// Row y=12: Conqueror's Will aura (always on in the game), facing N, S, E, W (x 3 7 11 15); resting (19);
//   turning each second (23). (24,10): the aura alone, west / north each 0.5 s (client case conqueror).
// Row y=7: Endurance flash each second, facing S (3) and E (7); Obliteration warning each second, range 1 2 3 3
//   (13); Domination: reappearance each second, with domination each 2 s (20).
// Row y=3: hooks hook punch jab uppercut kick each second (2 4 6 8 10); dash trail east (13-15);
//   uppercut lift each 2 s (18); xeno_warning violet on 3 turfs each 2 s (21-23).
#define SECONDS *10
#define COLOR_VIOLET "#B900F7"
#define COLOR_BLACK "#000000"
#define ABOVE_MOB_LAYER 4.1
#define BELOW_MOB_LAYER 3.7
#define ABOVE_NORMAL_TURF_LAYER 2.08
#define ABOVE_ALL_MOB_LAYER 4.7
#define SINE_EASING 2

/world
	view = "25x15"
	maxx = 25
	maxy = 15
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'body.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/conq
	icon = 'conqueror.dmi'
	icon_state = "Conqueror Walking"
	pixel_x = -16
	layer = 4
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/obj/human
	icon = 'body.dmi'
	icon_state = "human"
	layer = 4
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

// effects/particle_holder.dm
/obj/holder
	mouse_opacity = 0
	layer = ABOVE_ALL_MOB_LAYER
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/holder/New(loc, ptype, owner)
	..()
	particles = new ptype
	owner:vis_contents |= src

/particles/conqueror_will
	icon = 'conqueror_particles.dmi'
	icon_state = "Conqueror2"
	width = 96
	height = 96
	count = 5
	spawning = 1
	lifespan = 3
	fade = 3
	grow = 0.12
	color = COLOR_VIOLET

/particles/conqueror_endurance
	icon = 'conqueror_particles.dmi'
	width = 96
	height = 96
	count = 1
	spawning = 1
	lifespan = 1

/proc/closest_cardinal_dir(dir)
	if(dir & NORTH)
		return NORTH
	if(dir & SOUTH)
		return SOUTH
	return dir

// conqueror_will/adjust_particles
/proc/will_adjust(obj/holder/h, obj/conq/m, new_dir)
	h.particles.icon_state = "[m.icon_state][closest_cardinal_dir(new_dir)]"
	h.layer = m.layer - 0.01
	h.pixel_y = m.pixel_y + 19
	switch(new_dir)
		if(WEST)
			h.pixel_x = m.pixel_x + 34
		if(EAST)
			h.pixel_x = m.pixel_x + 30
		else
			h.pixel_x = m.pixel_x + 32

// conqueror_endurance/adjust_particles
/proc/endurance_adjust(obj/holder/h, obj/conq/m)
	h.particles.icon_state = "Conqueror Blocking[closest_cardinal_dir(m.dir)]"
	h.layer = m.layer + 0.01
	h.pixel_y = m.pixel_y + 16
	h.pixel_x = m.pixel_x + 32
	h.alpha = initial(h.alpha)
	animate(h, alpha = 0, time = 0.2 SECONDS)

/obj/effect/temp_visual
	icon_state = "nothing"
	layer = ABOVE_MOB_LAYER
	mouse_opacity = 0
	var/duration = 1 SECONDS
	var/randomdir = TRUE

/obj/effect/temp_visual/New()
	..()
	if(randomdir)
		dir = pick(NORTH, SOUTH, EAST, WEST)
	spawn(duration)
		loc = null

/obj/effect/temp_visual/conqueror
	layer = ABOVE_MOB_LAYER
	vis_flags = VIS_INHERIT_PLANE

/obj/effect/temp_visual/conqueror/dash_trail
	icon = 'conqueror_particles.dmi'
	icon_state = "Conqueror Trail"
	pixel_x = -16
	alpha = 200
	color = COLOR_VIOLET
	layer = BELOW_MOB_LAYER
	duration = 5
	animate_movement = SLIDE_STEPS
	randomdir = FALSE

/obj/effect/temp_visual/conqueror/dash_trail/New(loc, new_dir)
	..()
	animate(src, alpha = 0, time = duration)
	if(new_dir)
		dir = new_dir

/obj/effect/temp_visual/conqueror/hook
	layer = ABOVE_MOB_LAYER
	icon = 'hooks.dmi'
	icon_state = "conqueror_hook"
	pixel_x = -16
	pixel_y = -16
	duration = 2.5

/obj/effect/temp_visual/conqueror/hook/New()
	..()
	var/matrix/current_matrix = matrix()
	transform = current_matrix.Scale(0.8, 0.8)
	animate(src, time = duration + 1, alpha = 55)

/obj/effect/temp_visual/conqueror/hook/punch
	icon_state = "conqueror_punch"
	duration = 4
	pixel_x = 4
	pixel_y = 3

/obj/effect/temp_visual/conqueror/hook/jab
	icon_state = "conqueror_jab"
	duration = 4

/obj/effect/temp_visual/conqueror/hook/uppercut
	icon_state = "conqueror_uppercut"
	duration = 5
	pixel_y = 2

/obj/effect/temp_visual/conqueror/hook/kick
	icon_state = "conqueror_kick"
	duration = 5

/obj/effect/temp_visual/conqueror/reappearance
	icon = 'reappearance.dmi'
	icon_state = "reappearance"
	duration = 6
	pixel_x = -49
	pixel_y = -30

/obj/effect/temp_visual/conqueror/domination
	icon = 'conqueror_domination.dmi'
	icon_state = "domination"
	duration = 7
	pixel_x = -70
	pixel_y = -28

/obj/effect/temp_visual/xeno_warning
	icon = 'xeno_effects.dmi'
	icon_state = "generic_warning"
	layer = BELOW_MOB_LAYER

/obj/effect/temp_visual/xeno_warning/New(loc, _duration = 0.5 SECONDS, _color = COLOR_VIOLET)
	duration = _duration
	..()
	color = _color
	animate(src, time = duration - 0.5 SECONDS)
	animate(alpha = 0, time = 0.5 SECONDS, easing = CIRCULAR_EASING|EASE_OUT)

/obj/effect/obliteration_warning
	icon = 'warning160.dmi'
	icon_state = "obliteration_warning"
	mouse_opacity = 0
	vis_flags = VIS_INHERIT_PLANE|VIS_INHERIT_LAYER
	appearance_flags = TILE_BOUND
	alpha = 0
	layer = ABOVE_NORMAL_TURF_LAYER
	color = COLOR_VIOLET

// conqueror_obliteration/process
/proc/obliteration_step(obj/effect/obliteration_warning/w, ability_range)
	var/matrix/new_matrix = matrix()
	var/effect_scale = 0.2 + (ability_range * 0.4)
	new_matrix.Scale(effect_scale, effect_scale)
	new_matrix.Translate(-49, -64)
	animate(w, time = 0, alpha = 255, color = initial(w.color), transform = new_matrix, flags = ANIMATION_END_NOW)
	animate(time = 1 SECONDS, alpha = 0, color = COLOR_BLACK)

// atoms/atom_movable.dm update_emissive_block(), EMISSIVE_BLOCK_UNIQUE (TGMC's xenos): the mob's render_target is its
// ref, and an emissive blocker (render_steps.dm) with that render_source is its overlay on EMISSIVE_PLANE (13)
/proc/emissive_unique(obj/conq/m)
	m.render_target = ref(m)
	var/mutable_appearance/blocker = new()
	blocker.render_source = m.render_target
	blocker.appearance_flags = KEEP_APART|KEEP_TOGETHER|RESET_COLOR|RESET_TRANSFORM
	blocker.color = list(0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,1, 0,0,0,0)
	blocker.plane = 13
	blocker.layer = FLOAT_LAYER
	m.overlays += blocker.appearance

/proc/conq(x, y, d = SOUTH)
	var/obj/conq/m = new(locate(x, y, 1))
	m.dir = d
	return m

/proc/will(obj/conq/m)
	var/obj/holder/h = new(null, /particles/conqueror_will, m)
	will_adjust(h, m, m.dir)
	return h

/world/New()
	..()
	var/x = 3
	for(var/d in list(NORTH, SOUTH, EAST, WEST))
		will(conq(x, 12, d))
		x += 4
	var/obj/conq/rest = conq(19, 12)
	rest.icon_state = "Conqueror Sleeping"
	will(rest)
	var/obj/conq/turner = conq(23, 12)
	var/obj/holder/th = will(turner)
	spawn(0)
		for(var/i = 0, , i++)
			sleep(1 SECONDS)
			turner.dir = list(NORTH, EAST, SOUTH, WEST)[i % 4 + 1]
			will_adjust(th, turner, turner.dir)

	// T78 test emitter, no mob: the Will aura turns west / north each 0.5 s. BYOND keeps the live particles (and
	// their old image) when icon_state changes; they fade over their 0.3 s life.
	var/obj/conq/ghost = conq(24, 10, WEST)
	ghost.icon = null
	var/obj/holder/gh = will(ghost)
	spawn(0)
		for(var/i = 0, , i++)
			sleep(5)
			ghost.dir = i % 2 ? WEST : NORTH
			will_adjust(gh, ghost, ghost.dir)

	// Icon animation phase of a new obj: a new one each 0.7 s at (25,1), 8 frames of 0.1 s, gone after 0.6 s;
	// a play-once one at (25,3). -D NEWLOOK: each a new colour (a new appearance).
	spawn(0)
		for()
			var/obj/p = new(locate(25, 1, 1))
			p.icon = 'phase.dmi'
			p.icon_state = "phase"
			#ifdef NEWLOOK
			p.color = rgb(255, 255, 255 - (world.time / 7) % 200)
			#endif
			var/obj/once = new(locate(25, 3, 1))
			once.icon = 'phase.dmi'
			once.icon_state = "phase1"
			spawn(6)
				p.loc = null
				once.loc = null
			sleep(7)

	var/list/endurance = list()
	for(var/d in list(SOUTH, EAST))
		var/obj/conq/m = conq(d == SOUTH ? 3 : 7, 7, d)
		var/obj/holder/h = new(null, /particles/conqueror_endurance, m)
		endurance[h] = m
		endurance_adjust(h, m)

	// As in the game: the Will and Endurance holders and the three xeno_wounds vis objs come first
	var/obj/conq/ob = conq(13, 7)
	will(ob)
	var/obj/holder/oe = new(null, /particles/conqueror_endurance, ob)
	endurance_adjust(oe, ob)
	for(var/i in 1 to 3)
		var/obj/wound = new
		wound.icon = 'conqueror.dmi'
		wound.icon_state = "none"
		wound.vis_flags = VIS_INHERIT_DIR|VIS_INHERIT_ID|VIS_INHERIT_PLANE
		wound.layer = 4.1
		ob.vis_contents += wound
	var/obj/effect/obliteration_warning/w = new
	ob.vis_contents += w
	emissive_unique(ob)
	var/obj/human/lift = new(locate(18, 3, 1))

	// Outline filters on a Conqueror as the game's (render_target as above): transfer plasma
	// (xenomorph/abilities.dm, outline 1 #B800B8) at (5,10); overheal (damage_procs.dm, outline 4 #60ce6f60) at (9,10)
	var/obj/conq/tp = conq(5, 10)
	will(tp)
	emissive_unique(tp)
	tp.filters += filter(type = "outline", size = 1, color = "#B800B8")
	var/obj/conq/oh = conq(9, 10, EAST)
	will(oh)
	emissive_unique(oh)
	oh.filters += filter(type = "outline", size = 4, color = "#60ce6f60")

	spawn(0)
		for(var/i = 0, , i++)
			sleep(1 SECONDS)
			for(var/obj/holder/h in endurance)
				endurance_adjust(h, endurance[h])
			obliteration_step(w, min(3, i + 1))
			new /obj/effect/temp_visual/conqueror/hook(locate(2, 3, 1))
			new /obj/effect/temp_visual/conqueror/hook/punch(locate(4, 3, 1))
			new /obj/effect/temp_visual/conqueror/hook/jab(locate(6, 3, 1))
			new /obj/effect/temp_visual/conqueror/hook/uppercut(locate(8, 3, 1))
			new /obj/effect/temp_visual/conqueror/hook/kick(locate(10, 3, 1))
			for(var/tx in 13 to 15)
				new /obj/effect/temp_visual/conqueror/dash_trail(locate(tx, 3, 1), EAST)
			// Domination: the reappearance alone where the Conqueror goes, both where it comes back
			new /obj/effect/temp_visual/conqueror/reappearance(locate(20, 7, 1))
			if(i % 2 == 0)
				new /obj/effect/temp_visual/conqueror/domination(locate(20, 7, 1))
				for(var/tx in 21 to 23)
					new /obj/effect/temp_visual/xeno_warning(locate(tx, 3, 1), 1.2 SECONDS, COLOR_VIOLET)
				// conqueror_will/combo_uppercut: immobilize_duration 1.2 s
				animate(lift, pixel_y = lift.pixel_y + 70, time = 12 * 0.3, easing = SINE_EASING|EASE_OUT, flags = ANIMATION_PARALLEL)
				animate(time = 12 * 0.4)
				animate(pixel_y = lift.pixel_y - 70, time = 12 * 0.3, easing = SINE_EASING|EASE_IN)

// TGMC's emissive plane master: drawn into a render target, not on the map
/obj/emissive_plane
	plane = 13
	appearance_flags = PLANE_MASTER
	render_target = "*emissive"
	screen_loc = "1,1"

/mob/Login()
	..()
	client.screen += new /obj/emissive_plane
	loc = locate(13, 8, 1)
