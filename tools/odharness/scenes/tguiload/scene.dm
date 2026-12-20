// TGUI's first window for a player with no files in the cache (TG-18): the page loads a 3 MB bundle sent by
// browse_rsc() as tgui.dm does (Byond.loadJs: a script tag, on error try again after a wait), then says "ready".
// Each run has new file names, so files cached earlier do not count. 2 s after the first is ready, the same files
// open again in another window (warm).
// 1 s after the cold window opens, while its bundle is on its way, a side window loads a small file that came first
// (WEB-41: a wait for the bundle on the browser's IO thread held every other page's files back).
// Verb stall (the test calls it after the warm open): a 1.2 MB file the test holds up for 7 s on its way (all the
// client's packets dropped, so no acks: no part comes). The page must wait for it, not give up (one try).
// Log: events_<engine>.txt, a line "open=<n>;ms=<ms from browse to ready>;tries=<script loads>;bytes=<size>" and
// "side=<ms from browse to ready>;bundle=<0 or 1: the cold bundle was ready then>".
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
var/global/side
var/global/stall
var/global/opens = 0
var/global/opened_at
var/global/side_at
var/global/cold_ready = 0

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
	var/side_path = "data/tguiload/side.js"
	fdel(side_path)
	text2file("window.sideNonce='[nonce]';", side_path)
	side = fcopy_rsc(side_path)
	var/stall_path = "data/tguiload/stall.js"
	fdel(stall_path)
	var/list/stall_parts = list("window.bundleNonce='[nonce]';")
	for(var/i in 1 to 14000)
		stall_parts += "var s[i]='[nonce] [i] padding of the file held up on its way to the client';"
	text2file(jointext(stall_parts, "\n"), stall_path)
	stall = fcopy_rsc(stall_path)

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/page(n, file)
	return {"<html><head></head><body style="background:#22aa66">
<script>
var tries = 0;
function load() {
	tries++;
	var s = document.createElement("script");
	s.src = "[file]";
	s.onload = function() { location.href = "byond://?ready=[n]&tries=" + tries + "&ok=" + (window.bundleNonce == "[nonce]"); };
	s.onerror = function() { document.head.removeChild(s); setTimeout(load, 500); };
	document.head.appendChild(s);
}
load();
</script></body></html>"}

/proc/side_page()
	return {"<html><head></head><body style="background:#2266aa">
<script src="side[nonce].js"></script>
<script>location.href = "byond://?side=" + (window.sideNonce == "[nonce]");</script>
</body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	open()

/mob/proc/open()
	opens++
	if(opens == 1)
		src << browse_rsc(side, "side[nonce].js")
	src << browse_rsc(bundle, "tgui.bundle[nonce].js")
	opened_at = world.timeofday
	src << browse(page(opens, "tgui.bundle[nonce].js"), "window=tgload[opens];size=300x200")
	if(opens == 1)
		spawn(10)
			side_at = world.timeofday
			src << browse(side_page(), "window=tgside;size=200x100")

/mob/verb/again()
	open()

/mob/verb/stall()
	opens++
	src << browse_rsc(stall, "stall[nonce].js")
	opened_at = world.timeofday
	src << browse(page(opens, "stall[nonce].js"), "window=tgload[opens];size=300x200")

/client/Topic(href, list/href_list)
	if(href_list["side"])
		note("side=[(world.timeofday - side_at) * 100];ok=[href_list["side"]];bundle=[cold_ready]\n")
		return
	if(href_list["ready"])
		note("open=[href_list["ready"]];ms=[(world.timeofday - opened_at) * 100];tries=[href_list["tries"]];ok=[href_list["ok"]]\n")
		// The same files again in a new window: the warm case
		if(href_list["ready"] == "1")
			cold_ready = 1
			spawn(20)
				mob.open()
		return
	..()
