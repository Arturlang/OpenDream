// TGMC screen code that showed wrong on OD: buildmode button grid (screen_loc maths on locals),
// lobby hover colour (atom_colours list with a set len), and screen_loc defaults of subtypes.
#define FLOOR(x, y) ( round((x) / (y)) * (y) )
#define TEMPORARY_COLOR_PRIORITY 2
#define FIXED_COLOR_PRIORITY 4
#define COLOR_PRIORITY_AMOUNT 4

/atom/movable/screen
	var/list/atom_colours

/atom/movable/screen/proc/add_atom_colour(coloration, colour_priority)
	if(!atom_colours || !length(atom_colours))
		atom_colours = list()
		atom_colours.len = COLOR_PRIORITY_AMOUNT
	if(!coloration)
		return
	if(colour_priority > length(atom_colours))
		return
	atom_colours[colour_priority] = coloration
	update_atom_colour()

/atom/movable/screen/proc/remove_atom_colour(colour_priority, coloration)
	if(!atom_colours)
		atom_colours = list()
		atom_colours.len = COLOR_PRIORITY_AMOUNT
	if(colour_priority > length(atom_colours))
		return
	if(coloration && atom_colours[colour_priority] != coloration)
		return
	atom_colours[colour_priority] = null
	update_atom_colour()

/atom/movable/screen/proc/update_atom_colour()
	if(!atom_colours)
		atom_colours = list()
		atom_colours.len = COLOR_PRIORITY_AMOUNT
	color = null
	for(var/C in atom_colours)
		if(islist(C))
			var/list/L = C
			if(length(L))
				color = L
				return
		else if(C)
			color = C
			return

/atom/movable/screen/bm
	screen_loc = "NORTH,WEST"
/atom/movable/screen/bm/b1
	screen_loc = "NORTH,WEST+1"
/atom/movable/screen/bm/b2
	screen_loc = "NORTH,WEST+2"
/atom/movable/screen/bm/b2/b3

/datum/bmode
	var/switch_width = 4

/datum/bmode/proc/grid(count)
	. = list()
	var/pos_idx = 0
	for(var/i in 1 to count)
		var/x = pos_idx % switch_width
		var/y = FLOOR(pos_idx / switch_width, 1)
		var/atom/movable/screen/bm/B = new
		B.screen_loc = "NORTH-[(1 + 0.5 + y*1.5)],WEST+[0.5 + x*1.5]"
		. += B
		pos_idx++

/proc/regress_run()
	var/datum/bmode/D = new
	var/n = 0
	for(var/atom/movable/screen/bm/B in D.grid(10))
		regress_log("grid [++n]", B.screen_loc)

	for(var/T in list(/atom/movable/screen/bm, /atom/movable/screen/bm/b1, /atom/movable/screen/bm/b2, /atom/movable/screen/bm/b2/b3))
		var/atom/movable/screen/S = new T
		regress_log("[T] screen_loc", S.screen_loc)
	// A write on one instance must not change the default of another
	var/atom/movable/screen/bm/b1/X = new
	X.screen_loc = "CENTER"
	var/atom/movable/screen/bm/b1/Y = new
	regress_log("b1 after other write", Y.screen_loc)
	regress_log("b1 initial", initial(Y.screen_loc))

	var/atom/movable/screen/H = new
	H.add_atom_colour("#ff0000", FIXED_COLOR_PRIORITY)
	regress_log("colour fixed", H.color)
	H.add_atom_colour("#00ff00", TEMPORARY_COLOR_PRIORITY)
	regress_log("colour hover", H.color)
	H.remove_atom_colour(TEMPORARY_COLOR_PRIORITY, "#00ff00")
	regress_log("colour unhover", H.color)
	regress_log("colour list", json_encode(H.atom_colours))

	// Same proc on a second object: lists must be separate
	var/atom/movable/screen/H2 = new
	H2.add_atom_colour("#0000ff", FIXED_COLOR_PRIORITY)
	regress_log("colour second", H2.color)
	regress_log("colour first still", H.color)

	// Arithmetic on locals and args, as the fast paths see them
	var/a = 7
	var/b = 2
	regress_log("a/b", a / b)
	regress_log("a%b", a % b)
	regress_log("a-b*3", a - b * 3)
	regress_log("null+1", null + 1)
	regress_log("1-null", 1 - null)
	var/c
	c += 5
	regress_log("null local += 5", c)
	var/s = "x"
	s += "y"
	regress_log("text +=", s)
	var/k = 0
	for(var/i in 1 to 5)
		k++
	regress_log("k++ x5", k)
