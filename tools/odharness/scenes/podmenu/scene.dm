// TG-42 (/tg/: the supply pod launcher drops the FPS). The launcher is a tgui page with a map control (ByondUi,
// made by winset) that shows the pod bay: one screen object with the bay turfs in its vis_contents, a background
// fill, and a copy of the plane masters with relays at "<map>:CENTER" / "<map>:1,1" (plane_master_group/popup).
// Main map: 15x15 tiles of green floor through the plane master "*game" and its relay. Bay: tiles 20,2 to 24,6,
// blue, out of the main view. "podopen" / "podclose" open and close the page.

/world
	view = 7
	maxx = 26
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = 1

/turf/floor/blue
	icon_state = "mob"

/atom/movable/screen
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER
	mouse_opacity = 1 // its plane is clickable
	plane = 1
	render_target = "*game"
	screen_loc = "CENTER"

/atom/movable/screen/relay
	plane = 10
	render_source = "*game"
	screen_loc = "1,1"

/atom/movable/screen/fill
	icon = 'tiles.dmi'
	icon_state = "fill"
	plane = 1
	layer = 1
	screen_loc = "podmap:1,1 to 5,5"

/atom/movable/screen/camera
	plane = 1
	screen_loc = "podmap:1,1"

/world/New()
	..()
	for(var/turf/T in block(locate(20, 2, 1), locate(24, 6, 1)))
		new /turf/floor/blue(T)

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = 1

/mob/player/Login()
	..()
	name = "player"
	loc = locate(8, 8, 1)
	client.fps = 60
	client.screen += list(new /atom/movable/screen/plane_master, new /atom/movable/screen/relay)

/client/var/list/podscreen

/client/verb/podopen()
	src << browse({"<html><body style="margin:0;background:#202020"><div style="width:300px;height:300px"></div><script>
function call(url) {
	if (window.cef_to_byond)
		cef_to_byond("byond://" + url);
	else
		location.href = "byond://" + url;
}
call("winset?id=podmap&type=map&parent=podwin&pos=10,10&size=300x300&is-visible=true");
call("winset?id=podwin&is-visible=true&pos=700,100");
call("?podready=1");
</script></body></html>"}, "window=podwin;size=320x320")

/client/verb/podclose()
	src << browse(null, "window=podwin")
	screen -= podscreen
	podscreen = null

// No frame cap (with the probe's vsync off): many frames between the full draws of held maps
/client/verb/podfast()
	fps = 1000

// A change in the bay: the map control shows it (a held frame must not hide it)
/client/verb/podchange()
	for(var/turf/T in block(locate(20, 2, 1), locate(24, 6, 1)))
		T.color = "#000000"

/client/Topic(href, list/href_list)
	if(href_list["podready"])
		var/atom/movable/screen/plane_master/pm = new
		pm.screen_loc = "podmap:CENTER"
		var/atom/movable/screen/relay/r = new
		r.screen_loc = "podmap:1,1"
		var/atom/movable/screen/camera/cam = new
		cam.vis_contents += block(locate(20, 2, 1), locate(24, 6, 1))
		podscreen = list(pm, r, new /atom/movable/screen/fill, cam)
		screen += podscreen
		return
	..()
