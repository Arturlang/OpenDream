// BYOND shows a browse() popup as a window with a title bar: the title (the page's <title>, or the window name) and a
// close button. OD drew its own bar with the close button against the corner and no title.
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
	src << browse("<html><head><title>Popup title</title></head><body><p>Hello from a popup.</p></body></html>", "window=popone;size=260x160")
	src << browse("<html><body><p>No title tag.</p></body></html>", "window=poptwo;size=220x120;can_close=0")
	// TGMC View Variables: a title wider than the bar (BYOND, as Windows: cut, ending with "...")
	src << browse("<html><head><title>Captain Longname (\[mob_5019]) = /mob/living/carbon/human/species/robot</title></head><body><p>Long title.</p></body></html>", "window=popthree;size=260x160")
