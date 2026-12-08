// TGMC's character preview in the preferences window: a tgui page (browse popup) makes a map control in its
// window with winset (tgui ByondUi), and four screen objects show the mob there ("prefmap:N,1").
// The mob is KEEP_TOGETHER with an overlay, as a TGMC human.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"
	appearance_flags = KEEP_TOGETHER
	plane = -4

/mob/New()
	..()
	var/mutable_appearance/M = new
	// As TGMC's /mutable_appearance/New(): a bare one is on plane 0 (BYOND 516), and an overlay on another plane
	// than a KEEP_TOGETHER parent is drawn apart from its group
	M.plane = FLOAT_PLANE
	M.icon = 'arrow.dmi'
	M.icon_state = "dot"
	M.pixel_x = 8
	overlays += M

/client/New()
	. = ..()
	src << browse({"<html><body style="margin:0;background:#202020"><div id="m" style="width:400px;height:100px"></div><script>
function call(url) {
	if (window.cef_to_byond)
		cef_to_byond("byond://" + url);
	else
		location.href = "byond://" + url;
}
// as tgui ByondUi: winset(id, {type: map, parent: window, pos, size})
call("winset?id=prefmap&type=map&parent=prefwin&pos=20,20&size=400x100&is-visible=true");
call("winset?id=prefwin&is-visible=true&pos=100,100");
call("?prefready=1");
</script></body></html>"}, "window=prefwin;size=500x300")

/client/Topic(href, list/href_list)
	if(href_list["prefready"])
		show_previews()
		return
	..()

// TGMC show_character_previews(): one screen object per direction, the mob's appearance
/client/proc/show_previews()
	var/pos = 0
	for(var/D in list(NORTH, SOUTH, EAST, WEST))
		pos++
		var/obj/O = new
		O.appearance = mob.appearance
		O.dir = D
		// A dark grey tile (40,40,40): the control must show the icon's bytes, not lighter
		O.underlays += image('arrow.dmi', icon_state = "floor")
		O.screen_loc = "prefmap:[pos],1"
		screen += O

// T62: TGMC closes a TGUI window with browse(null) and later puts another page in the same window. On BYOND the
// closed window takes the map control the page made with it; OD kept it, and it drew over the next page.
/client/verb/reopen()
	src << browse(null, "window=prefwin")
	src << browse("<html><body style='background:#204020'>next page</body></html>", "window=prefwin;size=500x300")
