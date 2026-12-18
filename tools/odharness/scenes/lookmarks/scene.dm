// PERF-47: an opaque atom changes its look (an airlock opening and closing) far from the eye but in its PVS. The
// engine light's tiles are scanned again only when an opacity in them can have changed: before, any such look change
// anywhere scanned every light tile of every level (4-6 ms at a /tg/ multi-z hole); now its tile goes to the marks,
// read only by a layer whose tiles hold it. The eye stands at 6,8, the blinker at 44,8 (past the light's tile box).
/world
	view = "17x15"
	maxx = 50
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(6, 8, 1)
	client.fps = 60

/obj/blinker
	icon = 'tiles.dmi'
	icon_state = "crate"
	opacity = 1

/obj/blinker/New()
	..()
	spawn()
		while(src)
			icon_state = (icon_state == "crate") ? "floor" : "crate"
			sleep(3)

/world/New()
	..()
	od_light_plane(10, 1)
	new /obj/blinker(locate(44, 8, 1))
