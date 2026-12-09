// LOG-2: a browse() page shows a DMI state by its ref URL ([0x...]?state=), as tg's TGUI lists do. pageonly.dmi
// is on no atom, so the client has not loaded it when the page asks. OD threw on the CEF thread (Timer.Spawn in
// LoadResourceAsync) and the image did not load.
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
	var/r = "\ref['pageonly.dmi']"
	var/dat = "<html><head><title>Icons</title></head><body>"
	dat += "<img id='a' src='[r]?state=green&dir=2&frame=1'>"
	dat += "<img id='b' src='[r]?state=red&dir=2&frame=1'>"
	dat += "</body></html>"
	src << browse(dat, "window=icons;size=300x200")
