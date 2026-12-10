// TGUI's first open: the page hides its window, sets is-visible, then size and pos after a winget of pos.
// On OD the first open showed the window before the page was painted at its size: a white 400x400 box, then the
// page frame of another size. The reopen verb shows it again at another size, as a pooled TGUI window.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/tgui_page = {"<html><head><style>html,body{margin:0;height:100%;background:#22aa66;}</style>
<script>
var wantSize;
function call(q) { location.href = "byond://" + q; }
function later(f) { setTimeout(f, 0); }
function gotpos(v) {
	call("winset?id=tgtest&size=" + wantSize);
	later(function() { call("winset?id=tgtest&pos=100,80"); });
}
function show(size) {
	wantSize = size;
	call("winset?id=tgtest&is-visible=false");
	later(function() {
		call("winset?id=tgtest&is-visible=true");
		later(function() { call("winget?id=tgtest&property=pos&callback=gotpos"); });
	});
}
function reopen(size) {
	document.body.style.background = "#aa2266";
	show(size);
}
// NSV-5: tgui before BYOND 516's window.BYOND (BeeStation, NSV13) sends its messages with cef_to_byond(url)
function cefok() { document.title = "cef_to_byond ok"; }
window.addEventListener("DOMContentLoaded", function() {
	show("325x330");
	if (window.cef_to_byond)
		cef_to_byond("byond://?cefcheck=1");
});
</script></head><body></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(tgui_page, "window=tgtest;can_minimize=0;auto_format=0;titlebar=0;can_resize=0;")

/client/Topic(href, href_list)
	if(href_list["cefcheck"])
		src << output("", "tgtest.browser:cefok")
	return ..()

/mob/verb/reopen()
	winset(src, "tgtest", "is-visible=false")
	sleep(5)
	src << output("400x120", "tgtest.browser:reopen")
