// Icon animations across appearance changes that do not touch icon or icon_state (G10: /tg/ airlocks set opacity
// while "opening" plays). anim.dmi "cycle": red, green, blue, yellow, 0.5 s each, loops. "door": black, red, green,
// blue, yellow, white, 0.2 s each, played once (loop = 1), as an airlock's "opening". Client case "animrestart".
// "ctrl" (2,6): cycle, no change. "main" (4,6): cycle, opacity toggled each 0.3 s. "ovl" (6,6): no icon, cycle as an
// overlay, opacity toggled each 0.3 s. Every 3 s: "door" (4,3) gets icon_state "door", "doorovl" (6,3) gets its
// overlays rebuilt with a "door" overlay (as /tg/ update_overlays); 0.3 s later both change opacity, 0.7 s later name.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'anim.dmi'
	icon_state = "floor"

/mob
	icon = 'anim.dmi'
	icon_state = "dot"

/obj/a
	icon = 'anim.dmi'
	icon_state = "cycle"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/obj/a/C = new(locate(2, 6, 1))
	C.name = "ctrl"
	var/obj/a/M = new(locate(4, 6, 1))
	M.name = "main"
	var/obj/a/O = new(locate(6, 6, 1))
	O.name = "ovl"
	O.icon_state = null
	O.overlays += image('anim.dmi', "cycle")
	var/obj/a/D = new(locate(4, 3, 1))
	D.name = "door"
	D.icon_state = "floor"
	var/obj/a/DO = new(locate(6, 3, 1))
	DO.name = "doorovl"
	DO.icon_state = null
	spawn(0)
		while(TRUE)
			M.opacity = !M.opacity
			O.opacity = !O.opacity
			sleep(3)
	var/obj/a/DN = new(locate(8, 3, 1))
	DN.name = "doornew"
	DN.icon_state = null
	spawn(0)
		var/n = 0
		while(TRUE)
			D.icon_state = "door"
			DO.overlays.Cut()
			DO.overlays += image('anim.dmi', "door")
			// A new overlay appearance each time (its name differs)
			DN.overlays.Cut()
			var/image/I = image('anim.dmi', "door")
			I.name = "door overlay [n]"
			DN.overlays += I
			// "doornew" also changes its own icon_state
			DN.icon_state = "dot"
			sleep(3)
			D.opacity = !D.opacity
			DO.opacity = !DO.opacity
			sleep(4)
			n++
			D.name = "door[n]"
			DO.name = "doorovl[n]"
			sleep(18)
			D.icon_state = "floor"
			DO.overlays.Cut()
			DN.overlays.Cut()
			DN.icon_state = "floor"
			sleep(5)
