// TGUI's window geometry at a UI scale (tgui/packages/tgui/drag.ts): winset size and pos are in display pixels,
// CSS pixels times window.devicePixelRatio; it reads the place back as window.screenLeft times devicePixelRatio.
// The page asks for 300x200 CSS pixels as TGUI does, then reports what it got.
// Log: events_<engine>.txt
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/world/New()
	..()
	fdel("events_[ENGINE].txt")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

var/global/tgui_page = {"<html><head><style>html,body{margin:0;height:100%;background:#22aa66;}</style>
<script>
var dpr = window.devicePixelRatio || 1;
var out = "";
function call(q) { location.href = "byond://" + q; }
function later(f, ms) { setTimeout(f, ms || 0); }
function gotsize(v) {
	var s = (v && v.size) || v;
	if (s && s.x !== undefined) s = s.x + "x" + s.y;
	out += ";winget=" + s + ";inner=" + window.innerWidth + "x" + window.innerHeight;
	out += ";place=" + Math.round(window.screenLeft * dpr) + "," + Math.round(window.screenTop * dpr);
	call("?ev=" + encodeURIComponent(out));
}
function start() {
	out = "dpr=" + dpr + ";asked=" + Math.round(300 * dpr) + "x" + Math.round(200 * dpr);
	call("winset?id=tgscale&size=" + Math.round(300 * dpr) + "x" + Math.round(200 * dpr));
	later(function() { call("winset?id=tgscale&pos=" + Math.round(100 * dpr) + "," + Math.round(80 * dpr)); });
	later(function() { call("winget?id=tgscale&property=size&callback=gotsize"); }, 1000);
}
window.addEventListener("load", function() { later(start, 100); });
</script></head><body></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)

/mob/verb/open()
	src << browse(tgui_page, "window=tgscale;can_minimize=0;auto_format=0;titlebar=0;can_resize=0;")

/client/Topic(href, list/href_list)
	if(href_list["ev"])
		note(href_list["ev"])
		return
	..()
