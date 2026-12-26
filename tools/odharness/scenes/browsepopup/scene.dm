// BYOND shows a browse() popup as a window with a title bar: the title (the page's <title>, empty when it has none) and a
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

// TG-34: two popups by browse() in one go; the first page loads slower (a busy script before its load event).
// BYOND shows each popup at its browse() and puts it in front: the second is on top and has the keys.
// OD showed a popup when its page loaded, so the slow first page came over the second.
/mob/verb/zorder(n as num)
	var/busy = "<script>var t = Date.now(); while (Date.now() - t < 150) {}</script>"
	src << browse("<html><body style='background:#202020;color:#fff'>[busy]Slow first page [n].</body></html>", "window=zslow;size=240x140")
	src << browse("<html><body>Fast second page [n].</body></html>", "window=zfast;size=240x140")

/mob/verb/zclose()
	src << browse(null, "window=zslow")
	src << browse(null, "window=zfast")

// WEB-35: TGUI keeps its windows: hidden by winset when a UI closes, shown again by winset for the next UI (a
// tgui_alert from the VV window). A window made visible comes to the front, as BYOND (Windows shows it activated).
/mob/verb/zpoolmake()
	src << browse("<html><body style='background:#204020;color:#fff'>Pooled window (TGUI).</body></html>", "window=zpool;size=240x140;titlebar=0")

/mob/verb/zpoolhide()
	winset(src, "zpool", "is-visible=false")

/mob/verb/zpoolshow()
	winset(src, "zpool", "is-visible=true")

/mob/verb/zvv()
	src << browse("<html><head><title>VV</title></head><body>View variables window.</body></html>", "window=zvv;size=300x200")

/mob/verb/zpoolclose()
	src << browse(null, "window=zpool")
	src << browse(null, "window=zvv")
