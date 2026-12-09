// TGUI's first window for a player with no files in the cache (TG-18): the page loads a 3 MB bundle sent by
// browse_rsc() as tgui.dm does (Byond.loadJs: a script tag, on error try again after a wait), then says "ready".
// Each run has new file names, so files cached earlier do not count. 2 s after the first is ready, the same files
// open again in another window (warm).
// Log: events_<engine>.txt, a line "open=<n>;ms=<ms from browse to ready>;tries=<script loads>;bytes=<size>".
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

var/global/nonce
var/global/bundle
var/global/opens = 0
var/global/opened_at

/world/New()
	..()
	fdel("events_[ENGINE].txt")
	nonce = "[world.realtime][rand(100000, 999999)]"
	var/path = "data/tguiload/bundle.js"
	fdel(path)
	var/list/parts = list("window.bundleNonce='[nonce]';")
	// About 3 MB of script, as tgui.bundle.js
	for(var/i in 1 to 30000)
		parts += "var v[i]='[nonce] [i] padding of the bundle to make it as big as tgui.bundle.js';"
	text2file(jointext(parts, "\n"), path)
	bundle = fcopy_rsc(path)

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/page(n)
	return {"<html><head></head><body style="background:#22aa66">
<script>
var tries = 0;
function load() {
	tries++;
	var s = document.createElement("script");
	s.src = "tgui.bundle[nonce].js";
	s.onload = function() { location.href = "byond://?ready=[n]&tries=" + tries + "&ok=" + (window.bundleNonce == "[nonce]"); };
	s.onerror = function() { document.head.removeChild(s); setTimeout(load, 500); };
	document.head.appendChild(s);
}
load();
</script></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	open()

/mob/proc/open()
	opens++
	src << browse_rsc(bundle, "tgui.bundle[nonce].js")
	opened_at = world.timeofday
	src << browse(page(opens), "window=tgload[opens];size=300x200")

/mob/verb/again()
	open()

/client/Topic(href, list/href_list)
	if(href_list["ready"])
		note("open=[href_list["ready"]];ms=[(world.timeofday - opened_at) * 100];tries=[href_list["tries"]];ok=[href_list["ok"]]\n")
		// The same files again in a new window: the warm case
		if(href_list["ready"] == "1")
			spawn(20)
				mob.open()
		return
	..()
