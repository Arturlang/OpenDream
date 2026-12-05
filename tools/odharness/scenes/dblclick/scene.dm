// T21 (TGMC): a double click on an item of an input() list must choose it, as BYOND's list box does; OD needed OK.
// G1 (/tg/): TGUI lists choose on a double click (the page's dblclick event); OD sent each click to the browser as
// a single click, so the page got no dblclick. The "pick" verb opens the list; the result goes to events_od.txt.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/page = {"<html><head><style>html,body{margin:0;height:100%;background:#2266aa;}</style>
<script>
var clicks = 0, dbl = 0, details = new Array();
window.addEventListener("click", function(e) { clicks++; details.push(e.detail); });
window.addEventListener("dblclick", function(e) { dbl++; });
</script></head><body></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(page, "window=dbltest;size=300x200;can_minimize=0")

/mob/verb/pick()
	var/choice = input(src, "Pick one", "Pick") as null|anything in list("alpha", "beta", "gamma")
	text2file("pick=[choice];", "events_od.txt")
