// TGMC's animations (code/modules/animations/animation_library.dm, code/__HELPERS/matrices.dm,
// code/__HELPERS/unsorted.dm), copied as they are, each on an arrow named after its proc. Each is started again
// every 4 s from a reset look (the two endless spins start once). Client case "animations" samples them with the
// probe; compare with BYOND by eye with odh.py burst.
#define ANIMATION_PARALLEL 2
#define NONE 0
#define NOINTERACT 1
#define MOUSE_OPACITY_TRANSPARENT 0
#define SECONDS *10

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/atom/var/atom_flags = 0

/obj/arrow
	icon = 'arrow.dmi'
	icon_state = "arrow"

// TGMC shows a short overlay here; not part of what is checked
/proc/flick_overlay_view(image/I, atom/A, duration)

// ---- code/__HELPERS/matrices.dm ----
/atom/proc/SpinAnimation(speed = 10, loops = -1, clockwise = 1, segments = 3, parallel = TRUE)
	if(!segments)
		return
	var/segment = 360 / segments
	if(!clockwise)
		segment = -segment
	var/list/matrices = list()
	for(var/i in 1 to segments - 1)
		var/matrix/M = matrix(transform)
		M.Turn(segment * i)
		matrices += M
	var/matrix/last = matrix(transform)
	matrices += last

	speed /= segments

	if(parallel)
		animate(src, transform = matrices[1], time = speed, loops , flags = ANIMATION_PARALLEL)
	else
		animate(src, transform = matrices[1], time = speed, loops)
	for(var/i in 2 to segments) //2 because 1 is covered above
		animate(transform = matrices[i], time = speed)

/atom/proc/do_jitter_animation(jitteriness = 1000, jitter_duration = 2, jitter_loops = 6)
	var/amplitude = min(4, (jitteriness/100) + 1)
	var/pixel_x_diff = rand(-amplitude, amplitude)
	var/pixel_y_diff = rand(-amplitude/3, amplitude/3)
	var/final_pixel_x = initial(pixel_x)
	var/final_pixel_y = initial(pixel_y)
	animate(src, pixel_x = pixel_x + pixel_x_diff, pixel_y = pixel_y + pixel_y_diff , time = jitter_duration, loop = jitter_loops, flags = ANIMATION_PARALLEL)
	animate(pixel_x = final_pixel_x , pixel_y = final_pixel_y , time = jitter_duration, loop = jitter_loops)

// ---- code/__HELPERS/unsorted.dm ----
/atom/proc/Shake(pixelshiftx = 2, pixelshifty = 2, duration = 2.5 SECONDS, shake_interval = 0.02 SECONDS)
	var/initialpixelx = pixel_x
	var/initialpixely = pixel_y
	animate(src, pixel_x = initialpixelx + rand(-pixelshiftx,pixelshiftx), pixel_y = initialpixelx + rand(-pixelshifty,pixelshifty), time = shake_interval, flags = ANIMATION_PARALLEL)
	for (var/i in 3 to ((duration / shake_interval))) // Start at 3 because we already applied one, and need another to reset
		animate(pixel_x = initialpixelx + rand(-pixelshiftx,pixelshiftx), pixel_y = initialpixely + rand(-pixelshifty,pixelshifty), time = shake_interval)
	animate(pixel_x = initialpixelx, pixel_y = initialpixely, time = shake_interval)

// ---- code/modules/animations/animation_library.dm ----
/proc/animation_wrist_flick(atom/A, direction = 1, loop_num = 0) //-1 for a left spin.
	animate(A, transform = matrix(120 * direction, MATRIX_ROTATE), time = 1, loop = loop_num, easing = SINE_EASING|EASE_IN)
	animate(transform = matrix(240 * direction, MATRIX_ROTATE), time = 1)
	animate(transform = null, time = 2, easing = SINE_EASING|EASE_OUT)

/proc/animation_toss_snatch(atom/A)
	A.transform *= 0.75
	animate(A, alpha = 185, pixel_x = rand(-4,4), pixel_y = 18, pixel_z = 0, time = 3)
	animate(pixel_x = 0, pixel_y = 0, pixel_z = 0, time = 3)

/proc/animation_toss_flick(atom/A, direction = 1)
	A.transform *= 0.75
	animate(A, transform = matrix(120 * direction, MATRIX_ROTATE), alpha = 185, pixel_x = rand(-4,4), pixel_y = 18, time = 3, easing = SINE_EASING|EASE_IN)
	animate(transform = matrix(240 * direction, MATRIX_ROTATE), pixel_x = 0, pixel_y = 0, time = 2)

/proc/animation_flash_color(atom/A, flash_color = "#FF0000", speed = 3) //Flashes red on default.
	var/oldcolor = A.color
	animate(A, color = flash_color, time = speed)
	animate(color = oldcolor, time = speed)

/proc/animation_horror_flick(atom/A, flash_color = "#000000", speed = 4)
	animate(A, color = flash_color, time = speed)
	animate(color = "#FFFFFF", time = speed)
	var/image/I = image('arrow.dmi',A,"dot")
	flick_overlay_view(I, A, 7)

/proc/animatation_displace_reset(atom/A, x_n = 2, y_n = 2, speed = 3)
	var/x_o = initial(A.pixel_x)
	var/y_o = initial(A.pixel_y)
	animate(A, pixel_x = x_o+rand(-x_n, x_n), pixel_y = y_o+rand(-y_n, y_n), time = speed, easing = ELASTIC_EASING|EASE_IN)
	animate(pixel_x = x_o, pixel_y = y_o, time = speed, easing = CIRCULAR_EASING|EASE_OUT)

/proc/animation_teleport_quick_out(atom/A, speed = 10)
	animate(A, transform = matrix(0, 4, MATRIX_SCALE), alpha = 0, time = speed, easing = BACK_EASING)
	return speed

/proc/animation_teleport_quick_in(atom/A, speed = 10)
	A.transform = matrix(0, 4, MATRIX_SCALE)
	A.alpha = 0 //Start with transparency, just in case.
	animate(A, alpha = 255, transform = null, color = "#FFFFFF", time = speed, easing = BACK_EASING)

/proc/animation_teleport_magic_out(atom/A, speed = 6)
	animate(A, transform = matrix(1.5, 0, MATRIX_SCALE), time = speed, easing = BACK_EASING)
	animate(transform = matrix(0, 4, MATRIX_SCALE) * matrix(0, 6, MATRIX_TRANSLATE), color = "#FFFF00", time = speed, alpha = 100, easing = BOUNCE_EASING|EASE_IN)
	animate(alpha = 0, time = speed)
	var/image/I = image('arrow.dmi',A,"dot")
	flick_overlay_view(I, A, 9)
	return speed*3

/proc/animation_teleport_magic_in(atom/A, speed = 6)
	A.transform = matrix(0,3.5, MATRIX_SCALE)
	A.alpha = 0
	animate(A, alpha = 255, color = "#FFFF00", time = speed, easing = BACK_EASING)
	animate(transform = matrix(1.5, 0, MATRIX_SCALE), color = "#FFFFFF", time = speed, easing = CIRCULAR_EASING|EASE_OUT)
	animate(transform = null, time = speed-1)
	var/image/I = image('arrow.dmi',A,"dot")
	flick_overlay_view(I, A, 10)

/proc/animation_teleport_spooky_out(atom/A, speed = 6, sleep_duration = 0)
	animate(A, transform = matrix() * 1.5, color = "#551a8b", time = speed, easing = BACK_EASING)
	animate(transform = matrix() * 0.2, alpha = 100, color = "#000000", time = speed, easing = BACK_EASING)
	animate(alpha = 0, time = speed)
	var/image/I = image('arrow.dmi',A,"dot")
	flick_overlay_view(I, A, 9)
	return speed*3

/proc/animation_teleport_spooky_in(atom/A, speed = 4)
	A.transform *= 1.2
	A.alpha = 0
	animate(A, alpha = 255, color = "#551a8b", time = speed)
	animate(transform = null, color = "#FFFFFF", time = speed, easing = QUAD_EASING|EASE_OUT)
	var/image/I = image('arrow.dmi',A,"dot")
	flick_overlay_view(I, A, 10)

/proc/animation_destruction_fade(atom/A, speed = 12)
	A.atom_flags |= NOINTERACT
	A.mouse_opacity = MOUSE_OPACITY_TRANSPARENT //We don't want them to click this while the animation is still playing.
	A.density = FALSE //So it doesn't block anything.
	var/i = 1 + (0.1 * rand(1,5))
	animate(A, transform = matrix() * i, color = "#808080", time = speed, easing = SINE_EASING)
	animate(alpha = 0, time = speed)
	return speed

/proc/animation_destruction_knock_fade(atom/A, speed = 7, x_n = rand(10,18), y_n = rand(10,18))
	A.atom_flags |= NOINTERACT
	A.mouse_opacity = MOUSE_OPACITY_TRANSPARENT
	A.density = FALSE
	var/x_o = initial(A.pixel_x)
	var/y_o = initial(A.pixel_y)
	animate(A, transform = matrix() * 1.2,  alpha = 100, pixel_x = x_o + pick(x_n,-x_n), pixel_y = y_o + pick(y_n,-y_n), time = speed, easing = QUAD_EASING|EASE_IN)
	animate(transform = matrix(rand(45,90) * pick(1,-1), MATRIX_ROTATE), alpha = 0, time = speed, easing = SINE_EASING|EASE_OUT)
	return speed*2

/atom/proc/animation_spin(speed = 5, loop_amount = -1, clockwise = TRUE, sections = 3, anim_flags = NONE)
	if(!sections)
		return
	var/section = 360/sections
	if(!clockwise)
		section = -section
	var/list/matrix_list = list()
	for(var/i in 1 to sections-1)
		var/matrix/M = matrix(transform)
		M.Turn(section*i)
		matrix_list += M
	var/matrix/last = matrix(transform)
	matrix_list += last
	speed /= sections
	animate(src, transform = matrix_list[1], time = speed, loop_amount, flags = anim_flags)
	for(var/i in 2 to sections)
		animate(transform = matrix_list[i], time = speed)

// ---- the scene ----
var/list/repeated = list("do_jitter_animation", "Shake", "animation_wrist_flick", "animation_toss_snatch",
	"animation_toss_flick", "animation_flash_color", "animation_horror_flick", "animatation_displace_reset",
	"animation_teleport_quick_out", "animation_teleport_quick_in", "animation_teleport_magic_out",
	"animation_teleport_magic_in", "animation_teleport_spooky_out", "animation_teleport_spooky_in",
	"animation_destruction_fade", "animation_destruction_knock_fade")

/proc/start(obj/arrow/A)
	A.transform = null
	A.alpha = 255
	A.color = null
	A.pixel_x = 0
	A.pixel_y = 0
	switch(A.name)
		if("do_jitter_animation")
			A.do_jitter_animation()
		if("Shake")
			A.Shake()
		if("animatation_displace_reset") // rand(-2, 2) can give no move at all
			animatation_displace_reset(A, 8, 8)
		else
			call(text2path("/proc/[A.name]"))(A)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/list/arrows = list()
	var/x = 1
	var/y = 8
	for(var/name in list("SpinAnimation", "animation_spin") + repeated)
		var/obj/arrow/A = new(locate(x, y, 1))
		A.name = name
		arrows += A
		x++
		if(x > 9)
			x = 1
			y -= 2
	for(var/obj/arrow/A in arrows)
		if(A.name == "SpinAnimation")
			A.SpinAnimation()
		else if(A.name == "animation_spin")
			A.animation_spin()
	spawn(0)
		while(TRUE)
			for(var/obj/arrow/A in arrows)
				if(A.name in repeated)
					start(A)
			sleep(40)
