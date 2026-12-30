// Everything a savefile stores for an atom: overlays, underlays, filters, vis_contents, contents and appearance vars

// BYOND only stores whole appearances for games that need 516, and using vector() is enough for that
/proc/needs_516()
	return vector(1, 2)

/obj/thing
	name = "thing"
/obj/look
	name = "look"
	icon = 't.dmi'
	icon_state = "turf"
	color = "#ff0000"
	dir = 4
	alpha = 50
	plane = 5
	pixel_x = 3
	pixel_w = 2
	desc = "dd"
	overlays = list("inner")
/obj/presets
	overlays = list(/obj/look, 't.dmi', "st")
/obj/on_new
	New()
		..()
		overlays += "from new"
/obj/holder
	contents = newlist(/obj/thing)
/obj/vars
	var/tmp/temp = 1
	var/plain = 1
	var/list/L
	var/list/L2
	var/f1
	var/f2
/obj/own
	Write(savefile/F)
		..()
		F["mine"] << overlays
		F["first"] << overlays[1]
	Read(savefile/F)
		var/list/mine
		F["mine"] >> mine
		overlays = mine + F["first"] + "own read"
/obj/twice
	var/list/L = list(1)
	Write(savefile/F)
		F["a"] << L
		F["ref"] << L
	Read(savefile/F)
		var/list/a
		var/list/b
		var/list/c
		F["a"] >> a
		F["a"] >> b
		F["ref"] >> c
		regress_log("lists of one read", "[a == b] [a == c]")
/turf/floor
	New()
		..()
		regress_log("floor", "New")
	Read()
		regress_log("floor", "Read")
		..()
/turf/wall

var/savefile/S
var/list/look_vars = list("name", "icon", "icon_state", "desc", "dir", "layer", "opacity", "density", "gender", \
	"luminosity", "infra_luminosity", "suffix", "text", "mouse_drop_zone", "mouse_opacity", "override", "appearance_flags", \
	"pixel_x", "pixel_y", "pixel_z", "pixel_w", "glide_size", "invisibility", "maptext", "maptext_width", "maptext_height", \
	"maptext_x", "maptext_y", "color", "alpha", "blend_mode", "plane", "render_source", "render_target", "icon_w", "icon_z", \
	"mouse_over_pointer", "mouse_drag_pointer", "mouse_drop_pointer")

/proc/show(v)
	if(istype(v, /matrix) || islist(v))
		return json_encode(v)
	return "[v]"

// Vars that differ from a blank appearance
/proc/look(x)
	if(isnull(x))
		return "null"
	var/mutable_appearance/blank = new
	var/mutable_appearance/A = new(x)
	var/list/out = list()
	for(var/n in look_vars)
		// BYOND makes the appearance of a plain icon invisible when it loads it
		if(n == "invisibility" && A.invisibility == 1)
			continue
		if(show(A.vars[n]) != show(blank.vars[n]))
			out += "[n]=[show(A.vars[n])]"
	if(json_encode(A.transform) != json_encode(blank.transform))
		out += "transform=[json_encode(A.transform)]"
	for(var/o in A.overlays)
		out += "over([look(o)])"
	for(var/o in A.underlays)
		out += "under([look(o)])"
	for(var/f in A.filters)
		out += "filter [f:type]"
	return jointext(out, " ")

/proc/describe(atom/A)
	var/list/out = list("[A.type]")
	for(var/o in A.overlays)
		out += "over([look(o)])"
	for(var/o in A.underlays)
		out += "under([look(o)])"
	return jointext(out, " ") + " vis [length(A:vis_contents)] filters [length(A.filters)] in [length(A.contents)]"

/proc/again(name, thing)
	S[name] << thing
	var/x
	S[name] >> x
	return x

/proc/check(name, atom/A)
	regress_log("[name] before", describe(A))
	A = again(name, A)
	regress_log("[name] after", A ? describe(A) : "null")
	return A

// The text without the files
/proc/text_of(name)
	var/t = replacetext(S.ExportText("/[name]"), "\n", "|")
	var/at
	while((at = findtext(t, "filedata(")))
		t = copytext(t, 1, at) + "FILE" + copytext(t, findtext(t, "\"})", at) + 3)
	return replacetext(t, "\t", ">")

/proc/with(x)
	var/obj/O = new /obj/thing
	O.overlays += x
	return O

/proc/regress_run()
	S = new("looks.sav")
	kinds()
	each_var()
	order()
	filters()
	inside()
	references()
	turfs()
	overrides()
	direct()
	byond_text()
	reopened()

/proc/kinds()
	check("text", with("x"))
	check("file", with('t.dmi'))
	check("type", with(/obj/look))
	check("obj", with(new /obj/look))
	check("image of obj", with(image(new /obj/look)))
	var/image/I = image('t.dmi', "s")
	I.dir = 4
	I.overlays += "deep"
	I.color = "#123456"
	I.transform = matrix(2, 0, 3, 0, 2, 4)
	I.filters += filter(type = "blur", size = 2)
	check("image", with(I))
	check("MA", with(new /mutable_appearance(new /obj/look)))
	check("presets", new /obj/presets)
	check("on new", new /obj/on_new)
	var/obj/O = new /obj/on_new
	O.overlays.Cut()
	check("on new, cut", O)
	O = new /obj/presets
	O.overlays = list("only")
	check("presets, other", O)
	var/mob/M = new
	M.overlays += "x"
	check("mob", M)
	I = image('t.dmi', locate(1, 1, 1), "s")
	I.overlays += "x"
	I = again("saved image", I)
	regress_log("saved image", "[I.type] [I.loc] [I.icon_state] over [I.overlays.len]")

/proc/each_var()
	for(var/n in look_vars)
		var/mutable_appearance/M = new
		var/v = 5
		switch(n)
			if("name", "icon_state", "desc", "suffix", "text", "maptext", "render_source", "render_target")
				v = "v"
			if("icon")
				v = 't.dmi'
			if("gender")
				v = "male"
			if("color")
				v = "#123456"
			if("mouse_opacity")
				v = 2
			if("opacity", "density", "mouse_drop_zone", "override")
				v = 1
		M.vars[n] = v
		var/obj/O = again("var", with(M))
		regress_log("overlay's [n]", look(O.overlays[1]))
	var/mutable_appearance/M = new
	M.color = list(1,0,0,0, 0,1,0,0, 0,0,1,0.5, 0,0,0,1)
	var/obj/O = again("var", with(M))
	regress_log("overlay's color matrix", look(O.overlays[1]))

	O = new /obj/thing
	O.appearance_flags = KEEP_TOGETHER
	O.transform = matrix(1, 0, 5, 0, 1, 0)
	O.maptext = "<b>x</b>"
	O.color = list(1,0,0,0, 0,1,0,0, 0,0,1,0.5, 0,0,0,1)
	O.vis_flags = VIS_HIDE
	O = again("vars", O)
	regress_log("obj vars", "[look(O)] vis_flags [O.vis_flags]")

/proc/order()
	var/obj/O = new /obj/thing
	O.overlays += "1"
	O.overlays += "2"
	O.overlays += "1"
	O.underlays += "a"
	O.underlays += "1"
	check("order", O)
	regress_log("order text", text_of("order"))

/proc/filter_var(f, n)
	try
		switch(n)
			if("name")
				return "name=[f:name]"
			if("x")
				return "x=[f:x]"
			if("y")
				return "y=[f:y]"
			if("size")
				return "size=[f:size]"
			if("offset")
				return "offset=[f:offset]"
			if("color")
				return "color=[show(f:color)]"
			if("space")
				return "space=[f:space]"
			if("icon")
				return "icon=[f:icon]"
			if("blend_mode")
				return "blend_mode=[f:blend_mode]"
			if("flags")
				return "flags=[f:flags]"
	catch
		return "no [n]"

/proc/filters()
	var/obj/O = new /obj/thing
	O.filters += filter(type = "angular_blur", x = 1, y = 2, size = 3)
	O.filters += filter(type = "bloom", threshold = "#111111", size = 1, offset = 2, alpha = 100)
	O.filters += filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,0.5,0, 0,0,0,1, 0,0,0,0), space = FILTER_COLOR_HSV)
	O.filters += filter(type = "displace", x = 1, y = 2, size = 3, icon = 't.dmi')
	O.filters += filter(type = "drop_shadow", x = 1, y = 2, size = 3, offset = 1, color = "#00ff00")
	O.filters += filter(type = "layer", x = 1, y = 2, icon = 't.dmi', transform = matrix(2, 0, 0, 0, 2, 0), blend_mode = 1)
	O.filters += filter(type = "motion_blur", x = 1, y = 2)
	O.filters += filter(type = "outline", size = 1, color = "#ff0000")
	O.filters += filter(type = "ripple", x = 1, y = 2, size = 3)
	O.filters += filter(type = "wave", x = 1, y = 2, size = 3, name = "w")
	O = again("filters", O)
	for(var/f in O.filters)
		var/list/out = list()
		for(var/n in list("name", "x", "y", "size", "offset", "color", "space", "icon", "blend_mode", "flags"))
			out += filter_var(f, n)
		regress_log("filter [f:type]", jointext(out, " "))

/proc/inside()
	var/obj/O = new /obj/thing
	new /obj/thing(O)
	var/obj/C = new /obj/look(O)
	C.overlays += "inside"
	new /obj/thing(C)
	O = check("contents", O)
	for(C in O)
		regress_log("contents has", "[describe(C)] loc [C.loc == O]")
	var/mob/M = new
	new /obj/thing(M)
	check("mob's contents", M)
	O = new /obj/holder
	O.contents.Cut()
	check("emptied contents", O)
	O = new /obj/thing
	C = new /obj/thing
	C.overlays += "in vis"
	O.vis_contents += C
	O = check("vis_contents", O)
	regress_log("vis_contents has", describe(O.vis_contents[1]))

/proc/references()
	var/obj/vars/V = new
	V.temp = 5
	V.plain = 6
	V.overlays += "x"
	V.L = V.overlays.Copy()
	V.L2 = V.L
	V.f1 = 't.dmi'
	V.f2 = 't.dmi'
	V = check("vars and lists", V)
	regress_log("temp, plain, lists", "[V.temp] [V.plain] [V.L == V.L2] [look(V.L[1])] [V.f1] [V.f2]")
	regress_log("vars and lists text", text_of("vars and lists"))
	V.L = V.overlays
	V = again("a var with overlays", V)
	regress_log("a var with overlays", "[V.L] [V.L.len]")
	regress_log("a var with overlays text", text_of("a var with overlays"))
	S["two files"] << list('t.dmi', 't.dmi')
	regress_log("two files text", text_of("two files"))
	again("twice", new /obj/twice)
	regress_log("twice text", text_of("twice"))

/proc/turfs()
	var/turf/T = new /turf/floor(locate(2, 2, 1))
	T.name = "saved"
	T.overlays += "x"
	new /obj/thing(T)
	S["turf"] << T
	regress_log("turf text", text_of("turf"))
	T = new /turf/wall(locate(2, 2, 1))
	var/obj/O = new /obj/look(T)
	var/turf/R
	S["turf"] >> R
	regress_log("turf", "[R == locate(2, 2, 1)] [R.name] [describe(R)] has [R.contents[1]] old one's loc [O.loc]")
	S["turf twice"] << list(R, R)
	var/list/two
	S["turf twice"] >> two
	regress_log("turf twice", "[two[1] == two[2]] in [length(R.contents)]")

/proc/overrides()
	var/obj/own/O = new
	O.overlays += "x"
	check("own Write and Read", O)

/proc/direct()
	var/mutable_appearance/M = new
	M.icon_state = "q"
	M.dir = 4
	var/x = again("appearance", M.appearance)
	regress_log("appearance", look(x))
	regress_log("appearance text", text_of("appearance"))
	var/obj/O = with(image('t.dmi', "s", dir = 6))
	regress_log("overlays\[1\]", look(again("overlay", O.overlays[1])))
	M.overlays += "deep"
	x = again("list", list(M.appearance, "k" = M.appearance))
	regress_log("list of looks", "[look(x[1])], [look(x["k"])]")

// Text and older formats from BYOND
/proc/byond_text()
	S.ImportText("/", {"old = appearance(,"q",5,4,1,2,"tt",9)
no_type = mutable_appearance(appearance = /obj/nosuch, icon_state = "b", pixel_x = 3)
no_var = mutable_appearance(icon_state = "b", nosuch = 3, pixel_y = 4)
none = appearance()
"})
	for(var/n in list("old", "no_type", "no_var", "none"))
		var/x
		S[n] >> x
		regress_log("import [n]", look(x))
	S.ImportText("/", {"old_obj = object(".0")
	.0
		type = /obj/thing
		icon_state = "a"
		overlays = list(appearance(,"x"),object("",6))
		underlays = list(object("../overlays",6),null,5,"txt")
		transform = list(2,0,3,0,2,4)
"})
	var/obj/O
	S["old_obj"] >> O
	regress_log("import old_obj", "[describe(O)] [json_encode(O.transform)]")

/proc/reopened()
	S.Flush()
	del(S)
	S = new("looks.sav")
	for(var/n in list("image", "presets", "order", "contents", "vars and lists", "a var with overlays", "old_obj"))
		var/x
		S[n] >> x
		regress_log("reopened [n]", describe(x))
	var/obj/vars/V
	S["vars and lists"] >> V
	regress_log("reopened lists", "[V.L == V.L2] [V.f1] [V.f2]")
