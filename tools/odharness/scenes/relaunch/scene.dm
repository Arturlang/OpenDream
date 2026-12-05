// G16 (/tg/): tgchat's "Relaunch game" button does location.href = "byond://" + url (url from winget url), then
// Byond.command(".quit"). BYOND opens a new client on that server and the old one quits; OD only quit. The page
// relaunch() does the same as the button. Each login is counted in events_od.txt.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/page = {"<html><head><style>html,body{margin:0;height:100%;background:#22aa66;}</style>
<script>
var url = null;
function goturl(v) { url = v.url; }
location.href = "byond://winget?id=&property=url&callback=goturl";
function relaunch() {
	location.href = "byond://" + url;
	location.href = "byond://winset?command=.quit";
}
</script></head><body></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	text2file("login;", "events_od.txt")
	src << browse(page, "window=relaunch;size=300x200")
