// Relative "?query" links in browse() pages (VV, admin panels, player panel, TGMC's datum/browser UIs) are topics in
// BYOND, at any moment. OD took one as a topic only when its path matched the browser's live main-frame URL; else the
// navigation went on and the page reloaded (the link did nothing). Page "pagebrowser" (a marker: reloads change it):
//   now(tag): one "?rel=tag" navigation; two(tag): two in one script task; hashthen(tag): "#x", then "?rel=tag";
//   framego(tag): the iframe (a page sent by browse_rsc) navigates "?rel=tag";
//   loadnav: the page browse()d again, and the new page navigates "?rel=load" while it is still loading.
// The server writes each rel to events_od.txt ("rel=TAG"); the page reports its marker with odlog.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/sub_page = {"<html><body>sub<script>
function go(tag) { location.href = "?rel=" + tag; }
</script></body></html>"}

/proc/main_page(n, early)
	return {"<html><head><script>
var marker = "m[n]_" + Math.random();
function rep(t) { (new Image()).src = "byond://odlog?text=" + encodeURIComponent("probe:" + t); }
function now(tag) { location.href = "?rel=" + tag; }
function two(tag) { location.href = "?rel=" + tag + "a"; location.href = "?rel=" + tag + "b"; }
function hashthen(tag) { location.href = "#x"; setTimeout(function() { location.href = "?rel=" + tag; }, 100); }
function framego(tag) { frames\[0].go(tag); }
function mark() { rep("marker " + marker); }
function whole() { rep("whole " + (document.body && document.body.innerText.indexOf("end of page [n]") >= 0) + " " +
	(frames.length > 0 && typeof frames\[0].go == "function") + " " + document.readyState); }
[early ? "location.href = '?rel=load';" : ""]
</script></head><body>page [n]<iframe src="relsub.html" width="100" height="40"></iframe><p>end of page [n]</p></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("relsub.html")
	text2file(sub_page, "relsub.html")
	src << browse_rsc(file("relsub.html"), "relsub.html")
	src << browse(main_page(1, FALSE), "window=pagebrowser")

/mob/verb/loadnav()
	set hidden = 1
	src << browse(main_page(2, TRUE), "window=pagebrowser")

/client/Topic(href, href_list)
	if(href_list["rel"])
		text2file("rel=[href_list["rel"]]", "events_od.txt")
		return
	..()
