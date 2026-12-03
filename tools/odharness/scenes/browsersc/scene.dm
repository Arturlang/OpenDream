// browse_rsc() files that a page asks for (TGMC's chat panel and TGUI assets).
// sheet: made as TGMC makes spritesheet_chat.css: text2file, fcopy_rsc, fdel, then browse_rsc of the cache entry.
//   OD's cache entry read the deleted file: no data, nothing sent, the page asked for it every 0.5 s for ever.
// never: a file that never comes. Each ask blocked the client's browser IO thread 100 ms (each 2 s).
// big: browse_rsc just before the page asks; its data is on the way (50 ms lag). OD gave 404 at once.
// Names change each run, so files kept in the client's cache from an earlier run do not count.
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

var/global/nonce

/world/New()
	..()
	fdel("events_[ENGINE].txt")
	nonce = "[world.realtime][rand(100000, 999999)]"

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/page()
	return {"<html><head><link rel="stylesheet" href="asset.sheet[nonce].css"></head><body>
<div id="probe">x</div>
<script>
var out = "";
function sleep(ms) { return new Promise(function(r) { setTimeout(r, ms); }); }
async function timed(url) {
	var t = performance.now();
	var s = -1, n = 0;
	try { var r = await fetch(url, {cache: 'no-store'}); s = r.status; n = (await r.text()).length; } catch (e) {}
	return s + "/" + n + "/" + Math.round(performance.now() - t);
}
async function run() {
	out += "sheet=" + getComputedStyle(document.getElementById("probe")).width;
	out += ";never=";
	for (var i = 0; i < 8; i++) {
		out += (i ? "," : "") + await timed("asset.never[nonce].css?i=" + i);
		await sleep(400);
	}
	location.href = "byond://?big=1";
}
async function getbig() {
	out += ";big=" + await timed("asset.big[nonce].css");
	location.href = "byond://?ev=" + encodeURIComponent(out);
}
window.addEventListener("load", function() { run(); });
</script></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/path = "data/browsersc/sheet.css"
	fdel(path)
	text2file("#probe{display:inline-block;width:37px}", path)
	var/R = fcopy_rsc(path)
	fdel(path)
	src << browse_rsc(R, "asset.sheet[nonce].css")
	src << browse(page(), "window=rsctest;size=300x200")

/client/Topic(href, list/href_list)
	if(href_list["big"])
		var/path = "data/browsersc/big.css"
		fdel(path)
		var/list/parts = list()
		for(var/i in 1 to 1024)
			parts += "/* [nonce] padding line [i] of the big file, to make it take some packets */"
		text2file(jointext(parts, "\n"), path)
		src << browse_rsc(fcopy_rsc(path), "asset.big[nonce].css")
		src << output("", "rsctest.browser:getbig")
		return
	if(href_list["ev"])
		note(href_list["ev"])
		return
	..()
