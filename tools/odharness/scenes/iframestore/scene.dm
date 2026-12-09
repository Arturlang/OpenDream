// BUBBER-6: tgui's chat storage. A browse() page makes a hidden iframe from a storage address and does a HEAD
// fetch of it, as tgui's StorageProxy does. The test writes cdn.txt (address, then a token to store) first.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/list/cfg = splittext(file2text("cdn.txt"), "\n")
	var/page = file2text("page.html")
	page = replacetext(page, "\[CDN]", cfg[1])
	page = replacetext(page, "\[TOKEN]", length(cfg) > 1 ? cfg[2] : "")
	src << browse(page, "window=store;size=300x200")
