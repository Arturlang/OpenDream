// The embedded browser and the game thread (PERF-19, CEF on its own thread). The page in "pagebrowser":
//   a timer every 20 ms, a report each 50 ticks ("probe:tick N TIME");
//   keydown and mousedown reports ("probe:key CODE TIME", "probe:click X Y TIME");
//   navs(K): K byond:// topic navigations 10 ms apart (the server logs NAVTEST i);
//   relnavs(K): K relative "?navrel=i" navigations 50 ms apart: not byond://, so the page shim lets them go and the
//   browser's before-browse handler takes them (the server logs NAVREL i);
//   ww(): a byond://winset of the control's background, then a byond://winget of it ("probe:winget VALUE");
//   a CSS animation (paints all the time).
// Verbs: popups N (a browse() popup made and closed N times), resizes N (the control resized N times),
// hangpage (a popup whose page never finishes loading), busypage (the page's script never returns).

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/test_page = {"<html><head><style>
@keyframes spin { from { transform: rotate(0deg); } to { transform: rotate(360deg); } }
body { margin: 0; background: #224; color: #fff; }
#b { width: 60px; height: 60px; margin: 40px; background: #ee4; animation: spin 1s linear infinite; }
</style><script>
function rep(t) { (new Image()).src = "byond://odlog?text=" + encodeURIComponent("probe:" + t); }
var n = 0;
setInterval(function() { n++; if (n % 50 == 0) rep("tick " + n + " " + Date.now()); }, 20);
document.addEventListener("keydown", function(e) { rep("key " + e.keyCode + " " + Date.now()); });
document.addEventListener("mousedown", function(e) { rep("click " + e.clientX + " " + e.clientY + " " + Date.now()); });
function navs(k) {
	var i = 0;
	function step() { i++; location.href = "byond://?navtest=" + i; if (i < k) setTimeout(step, 10); }
	step();
}
function relnavs(k) {
	var i = 0;
	function step() { i++; location.href = "?navrel=" + i; if (i < k) setTimeout(step, 50); }
	step();
}
function wgot(v) { rep("winget " + JSON.stringify(v)); }
function ww() {
	location.href = "byond://winset?id=pagebrowser&background-color=%23123456";
	setTimeout(function() { location.href = "byond://winget?id=pagebrowser&property=background-color&callback=wgot"; }, 100);
}
</script></head><body><div id="b"></div><input id="t" style="width:200px"></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(test_page, "window=pagebrowser")

/mob/Topic(href, href_list)
	if(href_list["navtest"])
		world.log << "NAVTEST [href_list["navtest"]]"
		return
	..()

/client/Topic(href, href_list)
	if(href_list["navtest"])
		world.log << "NAVTEST [href_list["navtest"]]"
		return
	if(href_list["navrel"])
		world.log << "NAVREL [href_list["navrel"]]"
		return
	..()

/mob/verb/popups(n as num)
	set hidden = 1
	for(var/i in 1 to n)
		src << browse("<html><body>pop [i]</body></html>", "window=pop[i];size=200x150")
		sleep(1)
		src << browse(null, "window=pop[i]")
		sleep(1)
	world.log << "POPUPS done [n]"

/mob/verb/resizes(n as num)
	set hidden = 1
	for(var/i in 1 to n)
		winset(src, "pagebrowser", "size=[i % 2 ? "200x300" : "256x480"]")
		sleep(1)
	winset(src, "pagebrowser", "size=256x480")
	world.log << "RESIZES done [n]"

/mob/verb/focuspage()
	set hidden = 1
	winset(src, "pagebrowser", "focus=true")
	world.log << "FOCUSPAGE"

/mob/verb/hangpage()
	set hidden = 1
	src << browse("<html><body>wait<img src='http://10.255.255.1/x.png'></body></html>", "window=hangpop;size=200x150")
	world.log << "HANGPAGE"

/mob/verb/busypage()
	set hidden = 1
	src << browse("<html><body>busy<script>setTimeout(function() { while (true) {} }, 300);</script></body></html>", "window=busypop;size=200x150")
	world.log << "BUSYPAGE"
