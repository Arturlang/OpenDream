// An animation to looks the client does not have yet. Every 1.5 s the arrow is reset and, in the same tick, grows
// to a new size (never used before) and then fades out, as TGMC's animation_destruction_fade. The sprite state
// with the end look came first and waited for that look; when the look came, the animations had already started,
// and the end look became their base: the arrow showed its end look for the whole cycle.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	fps = 20

/turf
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/obj/arrow
	name = "arrow"
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob/Login()
	..()
	loc = locate(3, 2, 1)
	var/obj/arrow/A = new(locate(3, 3, 1))
	spawn(0)
		var/n = 0
		while(TRUE)
			n++
			A.transform = null
			A.alpha = 255
			A.color = null
			animate(A, transform = matrix() * (1.1 + n * 0.01), color = "#808080", time = 5)
			animate(alpha = 0, time = 5)
			sleep(15)
