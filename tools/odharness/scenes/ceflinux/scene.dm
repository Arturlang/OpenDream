// The page in "pagebrowser" ("probe:" reports come back through byond://odlog):
//   a timer every 20 ms, a report each 50 ticks ("probe:tick N TIME");
//   keydown and mousedown reports ("probe:key CODE TIME", "probe:click X Y TIME");
//   navs(K): K byond:// topic navigations 10 ms apart (the server logs NAVTEST i);
//   busy(MS): for MS ms the whole page repaints each frame (a full-size canvas, 4000 shapes a frame), so the browser
//   sends a full frame each time ("probe:busydone FRAMES");
//   busyui(MS): for MS ms, each frame 300 console messages, a title change and a cursor change: work for the
//   browser process's UI thread (the game thread with web.cef_thread off);
//   an input box "t" at the top left.
// Verbs: popups N (a popup made and closed N times), resizes N, tguilike (a popup that loads a script file sent by
// browse_rsc and builds its page from it: "probe:tgui ready NODES"), tguiclose.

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
body { margin: 0; background: #224; color: #fff; overflow: hidden; }
#t { position: absolute; left: 10px; top: 10px; width: 200px; }
#b { position: absolute; left: 40px; top: 60px; width: 60px; height: 60px; background: #ee4; animation: spin 1s linear infinite; }
#c { position: absolute; left: 0; top: 0; display: none; }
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
function busy(ms) {
	var c = document.getElementById("c");
	c.width = window.innerWidth; c.height = window.innerHeight; c.style.display = "block";
	var g = c.getContext("2d"), end = Date.now() + ms, frames = 0;
	function f() {
		frames++;
		for (var i = 0; i < 4000; i++) {
			g.fillStyle = "hsl(" + ((i * 7 + frames * 13) % 360) + ",80%,50%)";
			g.fillRect(Math.random() * c.width, Math.random() * c.height, 12, 12);
		}
		if (Date.now() < end) requestAnimationFrame(f);
		else { c.style.display = "none"; rep("busydone " + frames); }
	}
	requestAnimationFrame(f);
}
function busyui(ms) {
	var end = Date.now() + ms, frames = 0;
	function f() {
		frames++;
		for (var i = 0; i < 300; i++) console.log("busy " + i + " " + frames);
		document.title = "t" + frames;
		document.body.style.cursor = frames % 2 ? "pointer" : "default";
		if (Date.now() < end) requestAnimationFrame(f);
		else rep("busydone " + frames);
	}
	requestAnimationFrame(f);
}
</script></head><body><input id="t"><div id="b"></div><canvas id="c"></canvas></body></html>"}

var/global/tgui_js
var/global/tgui_page = {"<html><head><meta charset="utf-8"><style>
body { margin: 0; background: #252525; color: #ddd; font: 12px sans-serif; }
.row { padding: 2px 6px; border-bottom: 1px solid #333; } .btn { background: #40628a; padding: 1px 4px; }
</style></head><body><div id="root">loading</div>
<script>
function rep(t) { (new Image()).src = "byond://odlog?text=" + encodeURIComponent("probe:" + t); }
var s = document.createElement("script");
s.src = "ceflinux_tgui.js";
s.onerror = function() { rep("tgui error"); };
document.head.appendChild(s);
</script></body></html>"}

/world/New()
	..()
	// A script about the size of a small TGUI bundle: data rows, then code that builds the page from them
	var/list/parts = list("var DATA = \[")
	for(var/i in 1 to 4000)
		parts += "{id:[i],name:'item [i]',amount:[i * 3 % 97],desc:'some text for row [i] of the list'},"
	parts += "\];\n"
	parts += {"(function() {
	var root = document.getElementById("root"); root.textContent = "";
	var frag = document.createDocumentFragment();
	for (var i = 0; i < DATA.length; i++) {
		var d = document.createElement("div"); d.className = "row";
		d.innerHTML = "<span class='btn'>" + DATA\[i].id + "</span> " + DATA\[i].name + " x" + DATA\[i].amount + " " + DATA\[i].desc;
		frag.appendChild(d);
	}
	root.appendChild(frag);
	rep("tgui ready " + document.querySelectorAll(".row").length);
})();
"}
	tgui_js = jointext(parts, "")
	fdel("data/ceflinux/tgui.js")
	text2file(tgui_js, "data/ceflinux/tgui.js")

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(test_page, "window=pagebrowser")

/client/Topic(href, href_list)
	if(href_list["navtest"])
		world.log << "NAVTEST [href_list["navtest"]]"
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
		winset(src, "pagebrowser", "size=[i % 2 ? "300x400" : "640x640"]")
		sleep(1)
	winset(src, "pagebrowser", "size=640x640")
	world.log << "RESIZES done [n]"

/mob/verb/focuspage()
	set hidden = 1
	winset(src, "pagebrowser", "focus=true")
	world.log << "FOCUSPAGE"

/mob/verb/tguilike()
	set hidden = 1
	src << browse_rsc(file("data/ceflinux/tgui.js"), "ceflinux_tgui.js")
	src << browse(tgui_page, "window=tguilike;size=420x500")
	world.log << "TGUILIKE"

/mob/verb/tguiclose()
	set hidden = 1
	src << browse(null, "window=tguilike")
	world.log << "TGUICLOSE"
