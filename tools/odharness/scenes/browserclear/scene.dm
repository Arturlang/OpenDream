// TG-1 (/tg/ escape menu not see-through). tg's skin has the browser "mapwindow.escape_menu" over the map with
// background-color none and inner-background-color transparent; the page's html and body have a clear background
// and the menu draws a dark translucent dimmer. BYOND 516 (ref, inner-background-color): none is white,
// transparent shows the controls under it, a colour fills with that colour.
// Here: floor #C83C14 under three browsers. "menu" (transparent): top half rgba(0,0,0,0.5), bottom half clear.
// "plain" (none) and "blue" (#0000ff): pages with a clear background.
/world
	view = 6
	maxx = 13
	maxy = 13
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/menu_page = {"<html><head><style>html,body{margin:0;height:100%;background:transparent;}
#dim{height:50%;background:rgba(0,0,0,0.5);}</style></head><body><div id="dim"></div></body></html>"}

var/global/clear_page = {"<html><head><style>html,body{margin:0;height:100%;background:transparent;}</style></head>
<body></body></html>"}

/mob/Login()
	..()
	loc = locate(7, 7, 1)
	src << output(menu_page, "menu")
	src << output(clear_page, "plain")
	src << output(clear_page, "blue")
