// T32: TGUI's pages call the game with location.href = "byond://..." (helpers.min.js Byond.call, when there is no
// cef_to_byond), also while the page is still loading. This page asks to be shown from its head, before its body
// is parsed. OD cancelled that navigation in CEF, but Chromium had already stopped loading the page: the parser
// stopped, no load event, and the page never painted. The popup showed white when its show wait ran out (1 s), and
// stayed white. BYOND does not stop a page for a byond:// call. The page is green; at its load event OD puts its title in the title bar.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/early_page = {"<html><head><title>earlynav loaded</title>
<style>html,body{margin:0;height:100%;background:#22aa66;}</style>
<script>location.href = "byond://winset?id=tgslow&is-visible=true";</script>
</head><body><div id="x">body parsed</div></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(early_page, "window=tgslow;size=300x200;can_minimize=0;auto_format=0;titlebar=1;can_resize=0;")
