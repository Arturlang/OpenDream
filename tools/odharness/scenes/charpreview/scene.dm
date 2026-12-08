// RATWOOD-8 (Ratwood: the character sheet's preview sprites about 4x too large, outside the preview box, over the
// sheet's text). Ratwood's skin has the map control character_preview_map (pos 310,230, size 172x192,
// icon-size 64, zoom-mode distort, anchors 75,30 and 100,20) and show_character_previews()
// (code/modules/client/client_procs.dm:1199) puts a background at "character_preview_map:0,0 to 3,3" and one
// screen object per direction at 2,2 1,2 1,1 2,1. Here in the main window (the game has it in a skin window over
// a browser), each preview a solid colour: red 1,2, green 2,2, blue 1,1, yellow 2,1, the background grey.
// BYOND: the content (4x4 tiles, 64 px each) is centred in the control and cut at its edges.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'icons.dmi'
	icon_state = "floor"

/atom/movable/screen/char_preview
	icon = 'icons.dmi'

/client/New()
	. = ..()
	var/atom/movable/screen/char_preview/B = new
	B.icon_state = "bg"
	B.screen_loc = "character_preview_map:0,0 to 3,3"
	screen += B
	var/list/places = list("red" = "1,2", "green" = "2,2", "blue" = "1,1", "yellow" = "2,1")
	for(var/c in places)
		var/atom/movable/screen/char_preview/O = new
		O.icon_state = c
		O.layer = 10
		O.screen_loc = "character_preview_map:[places[c]]"
		screen += O
